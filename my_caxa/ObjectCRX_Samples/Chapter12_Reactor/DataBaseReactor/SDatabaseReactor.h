#pragma once
#include "dbmain.h"

CRX_DEFINE_NULL_CLSID(CSDatabaseReactor)

class CSDatabaseReactor :
	public CRxDbDatabaseReactor
{
public:        CRX_DECLARE_DYNAMIC(CSDatabaseReactor) ;
protected:     CRxDbDatabase *mpDatabase ;

public:
	CSDatabaseReactor (CRxDbDatabase *pDb =NULL);
	virtual ~CSDatabaseReactor();
	virtual void Attach(CRxDbDatabase *pDb) ;
	virtual void Detach() ;
	virtual CRxDbDatabase *Subject() const ;
	virtual bool IsAttached() const ;
public:
	virtual void objectAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
	virtual void objectModified(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
	virtual void objectErased(const CRxDbDatabase * dwg, const CRxDbObject * dbObj, CAXA::Boolean pErased);
	virtual void objectOpenedForModify(const CRxDbDatabase * dwg, const CRxDbObject
		* dbObj);
	virtual void headerSysVarWillChange(const CRxDbDatabase * dwg, const CxCHAR * name);
	virtual void headerSysVarChanged(const CRxDbDatabase * dwg, const CxCHAR * name, CAXA::Boolean bSuccess);
	virtual void objectReAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
	virtual void objectUnAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);

	// public:
// 	CSDatabaseReactor(void);
// 	~CSDatabaseReactor(void);
};

