#pragma once
#include "dbmain.h"

CRX_DEFINE_NULL_CLSID(CSDatabaseReactor)
class CSDatabaseReactor : public CRxDbDatabaseReactor
{

public:
	CRX_DECLARE_DYNAMIC(CSDatabaseReactor) ;

protected:
	//----- Pointer to the document this reactor instance belongs to.
	CRxDbDatabase *mpDatabase ;

public:
	CSDatabaseReactor (CRxDbDatabase *pDb =NULL) ;
	virtual ~CSDatabaseReactor () ;

	virtual void Attach (CRxDbDatabase *pDb) ;
	virtual void Detach () ;
	virtual CRxDbDatabase *Subject () const ;
	virtual bool IsAttached () const ;

public:
	// -----------------------------------------------------------------------------
	virtual void objectAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
public:
	// -----------------------------------------------------------------------------
	virtual void objectModified(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
public:
	// -----------------------------------------------------------------------------
	virtual void objectErased(const CRxDbDatabase * dwg, const CRxDbObject * dbObj, CAXA::Boolean pErased);
public:
	// -----------------------------------------------------------------------------
	virtual void objectOpenedForModify(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
public:
	// -----------------------------------------------------------------------------
	virtual void headerSysVarWillChange(const CRxDbDatabase * dwg, const CxCHAR * name);
public:
	// -----------------------------------------------------------------------------
	virtual void headerSysVarChanged(const CRxDbDatabase * dwg, const CxCHAR * name, CAXA::Boolean bSuccess);
public:
	// -----------------------------------------------------------------------------
	virtual void objectReAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
public:
	// -----------------------------------------------------------------------------
	virtual void objectUnAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj);
};

