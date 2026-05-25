#include "StdAfx.h"
#include "PipeAttribute.h"
#include <tchar.h>
#include "rxclass.h" 

//-----------------------------------------------------------------------------
CAXA::UInt32 CPipeAttribute::kCurrentVersionNumber =1 ;

//-----------------------------------------------------------------------------
CRX_IMPLEMENT_DYNCREATE(CPipeAttribute, CRxDbObject)


//-----------------------------------------------------------------------------
CPipeAttribute::CPipeAttribute (ICxCrxObject* i_pCrxObject) : CRxDbObject () 
{
	// 创建内核对象
	CreateDeriveBaseOject( CRX_DERIVEBASE_OBJECT, &m_pCrxObject );
	ATLASSERT( m_pCrxObject );
	m_pCrxObject->SetCrxPtr((ULONG_PTR)this);

	// 初始化变量
	m_dRadius = 120.0;
	m_dThickness = 10.0;
	m_dDeep = 2.4;
	_tcscpy(m_cMaterial,_T("水泥管"));
}



CPipeAttribute::~CPipeAttribute () {
}

//-----------------------------------------------------------------------------
 
CDraft::ErrorStatus CPipeAttribute::saveData(CRxDbDatabase* i_pDataBase, IStream *i_pStm)
{
	//
	assertReadEnabled () ;
	//----- Save parent class information first.
	CDraft::ErrorStatus es =CRxDbObject::saveData(i_pDataBase, i_pStm) ;
	if ( es != CDraft::eOk )
		return (es) ;
	//----- Object version number needs to be saved first
	CAXA::UInt32 iVersion = CPipeAttribute::kCurrentVersionNumber;
	i_pStm->Write( &iVersion, sizeof(iVersion), NULL );
	i_pStm->Write( &m_dRadius, sizeof( m_dRadius ), NULL );
	i_pStm->Write( &m_dThickness, sizeof( m_dThickness ), NULL );
	i_pStm->Write( &m_dDeep, sizeof( m_dDeep ), NULL );
	i_pStm->Write( &m_cMaterial, sizeof( m_cMaterial ), NULL );

	return CDraft::eOk;
}

CDraft::ErrorStatus CPipeAttribute::loadData(CRxDbDatabase* i_pDataBase, IStream *i_pStm)
{
	assertWriteEnabled () ;

	CAXA::UInt32 iVersion = 1;
	
	i_pStm->Read( &iVersion, sizeof(iVersion), NULL );
	CPipeAttribute::kCurrentVersionNumber = iVersion;

	i_pStm->Read( &m_dRadius, sizeof( m_dRadius ), NULL );
	i_pStm->Read( &m_dThickness, sizeof( m_dThickness ), NULL );
	i_pStm->Read( &m_dDeep, sizeof( m_dDeep ), NULL );
	i_pStm->Read( &m_cMaterial, sizeof( m_cMaterial ), NULL );

	return CDraft::eOk;
}

